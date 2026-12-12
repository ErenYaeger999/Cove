using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Cove;

// Query only when an individual app menu opens, on the caller's background STA.
// The Shell owns the history. Nothing here enumerates the global Recent folder,
// parses Jump List files, caches destinations or executes a shortcut.
internal static class DockRecent
{
    private const int Limit = 4;
    private enum Category { Recent, Frequent }

    [ComImport, Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28")]
    private class ApplicationDocumentLists { }

    [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int GetList(Category type, uint count, in Guid iid, out IObjectArray items);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out nint value);
        void GetParent(out nint parent);
        [PreserveSig] int GetDisplayName(uint format, out nint name);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,
            int capacity, nint findData, uint flags);
    }

    // A pin can match a window by executable alone. Never guess an AppID from
    // that path, the display name, or a group of unrelated applications.
    internal static string? Identity(DockApp app)
    {
        if (app.IsGroup) return null;
        string? id = app.Pin?.AppId;
        foreach (var window in app.Windows)
        {
            if (window.AppId is not { } other) continue;
            id ??= other;
            if (!id.Equals(other, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return id is { Length: > 0 and <= 128 } and not ("." or "..") &&
            id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '!') ? id : null;
    }

    internal static IReadOnlyList<string> Read(DockApp app)
    {
        if (Identity(app) is not { } id || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return [];
        IApplicationDocumentLists? lists = null;
        try
        {
            lists = (IApplicationDocumentLists)new ApplicationDocumentLists();
            if (lists.SetAppID(id) != 0) return []; // Otherwise the Shell could infer Cove's identity.
            return Select(Paths(lists, Category.Recent).Concat(Paths(lists, Category.Frequent)), LocalFile);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException) { return []; }
        finally { if (lists != null) Marshal.ReleaseComObject(lists); }
    }

    private static IEnumerable<string?> Paths(IApplicationDocumentLists lists, Category type)
    {
        IObjectArray? items = null;
        try
        {
            if (lists.GetList(type, Limit, typeof(IObjectArray).GUID, out items) != 0 || items == null ||
                items.GetCount(out uint count) != 0) yield break;
            Guid unknown = new("00000000-0000-0000-C000-000000000046");
            for (uint i = 0; i < count && i < Limit; i++)
            {
                object? item = null;
                try
                {
                    if (items.GetAt(i, unknown, out item) == 0) yield return Target(item);
                }
                finally { if (item != null) Marshal.ReleaseComObject(item); }
            }
        }
        finally { if (items != null) Marshal.ReleaseComObject(items); }
    }

    private static string? Target(object item)
    {
        if (item is IShellLinkW link)
        {
            // SLGP_RAWPATH only. Never Resolve, expand variables, or copy arguments.
            var path = new StringBuilder(260);
            return link.GetPath(path, path.Capacity, 0, 4) == 0 && path.Length < 259 ? path.ToString() : null;
        }
        if (item is not IShellItem file) return null;
        int hr = file.GetDisplayName(0x80058000, out nint name); // SIGDN_FILESYSPATH
        try { return hr == 0 ? Marshal.PtrToStringUni(name) : null; }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    internal static IReadOnlyList<string> Select(IEnumerable<string?> candidates, Func<string, bool> available)
    {
        var result = new List<string>(Limit);
        foreach (var path in candidates)
        {
            if (path is not { Length: >= 4 and <= 32767 } || !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\' || path.AsSpan(3).ContainsAny(":/*?\"<>|") ||
                path.Any(char.IsControl) || path[3..].Split('\\').Any(InvalidPart))
                continue;
            // Accept ordinary document and media files only, never launchers or nested links.
            if (Path.GetExtension(path).ToLowerInvariant() is not
                (".txt" or ".md" or ".log" or ".csv" or ".json" or ".xml" or ".pdf" or ".rtf" or
                 ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".ods" or ".odp" or
                 ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".heic" or ".tif" or ".tiff" or
                 ".mp3" or ".wav" or ".flac" or ".m4a" or ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm"))
                continue;
            if (result.Contains(path, StringComparer.OrdinalIgnoreCase) || !available(path)) continue;
            result.Add(path);
            if (result.Count == Limit) break;
        }
        return result;
    }

    private static bool InvalidPart(string component)
    {
        if (component.Length is 0 or > 255 || component[^1] is '.' or ' ') return true;
        // DOS device names remain special even with a document extension.
        int dot = component.IndexOf('.');
        string name = (dot < 0 ? component : component[..dot]).TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (name.Length == 4 && name[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(name[3]));
    }

    private static bool LocalFile(string path)
    {
        try
        {
            if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
            // Check each ancestor before touching its children. A local-looking
            // junction can redirect the rest of the path to a remote share.
            const FileAttributes skip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device;
            for (int i = 3; i < path.Length; i++)
                if (path[i] == '\\' && (File.GetAttributes(path[..i]) & skip) != 0) return false;
            return (File.GetAttributes(path) & (skip | FileAttributes.Directory)) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException) { return false; }
    }
}
